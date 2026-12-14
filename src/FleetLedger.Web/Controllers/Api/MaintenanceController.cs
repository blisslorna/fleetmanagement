using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.Common;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("financial.maintenance_view", "financial.maintenance", "fleet.view", "fleet.manage", "fleet.shifts")]
[Route("api/[controller]")]
public class MaintenanceController(IMaintenanceService maintenanceService, IFleetPushService? pushService = null) : ControllerBase
{
    private readonly IMaintenanceService _maintenanceService = maintenanceService;
    private readonly IFleetPushService? _pushService = pushService;

    private async Task NotifyMaintenanceChangedAsync()
    {
        if (_pushService == null) return;
        await _pushService.PushMaintenanceUpdateAsync();
        await _pushService.PushDashboardUpdateAsync();
    }

    [HttpGet]
    public async Task<IActionResult> GetRecords([FromQuery] int? vehicleId = null)
    {
        var filter = new MaintenanceFilterDto { VehicleId = vehicleId };
        var list = await _maintenanceService.GetMaintenanceRecordsAsync(filter);
        return Ok(list);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        var item = await _maintenanceService.GetMaintenanceByIdAsync(id);
        return item == null ? NotFound(new { message = "Maintenance record not found." }) : Ok(item);
    }

    [HttpGet("alerts")]
    public async Task<IActionResult> GetAlerts()
    {
        var alerts = await _maintenanceService.GetOverdueMaintenanceAlertsAsync();
        return Ok(alerts);
    }

    [HttpGet("unified")]
    public async Task<IActionResult> GetUnified(
        [FromQuery] int? vehicleId = null,
        [FromQuery] string? category = null,
        [FromQuery] string? status = null,
        [FromQuery] string? search = null)
    {
        var items = await _maintenanceService.GetUnifiedFeedAsync(vehicleId, category, status, search);
        return Ok(items);
    }

    [HttpGet("downtime/{id:int}")]
    public async Task<IActionResult> GetDowntimeById(int id)
    {
        var item = await _maintenanceService.GetUnifiedDowntimeByIdAsync(id);
        return item == null ? NotFound(new { message = "Vehicle downtime record not found." }) : Ok(item);
    }

    [HttpPost("downtime")]
    [RequirePermission("financial.maintenance", "fleet.shifts", "fleet.manage")]
    public async Task<IActionResult> CreateDowntime([FromBody] CreateDowntimeDto dto)
    {
        if (dto.AlsoLogMaintenanceCost && !HasMaintenanceFinancialPermission())
        {
            return StatusCode(403, new { success = false, message = "Posting repair costs or GL 5020 expenses requires financial.maintenance permission." });
        }

        try
        {
            var created = await _maintenanceService.CreateDowntimeAsync(dto);
            await NotifyMaintenanceChangedAsync();
            return Ok(created);
        }
        catch (InvalidOperationException ex)
        {
            return MapDomainError(ex.Message);
        }
    }

    [HttpPut("downtime/{id:int}")]
    [RequirePermission("financial.maintenance", "fleet.shifts", "fleet.manage")]
    public async Task<IActionResult> UpdateDowntime(int id, [FromBody] UpdateDowntimeDto dto)
    {
        if (dto.AlsoLogMaintenanceCost && !HasMaintenanceFinancialPermission())
        {
            return StatusCode(403, new { success = false, message = "Posting repair costs or GL 5020 expenses requires financial.maintenance permission." });
        }

        try
        {
            var effectiveDto = dto.Id == id ? dto : dto with { Id = id };
            var updated = await _maintenanceService.UpdateDowntimeAsync(effectiveDto);
            await NotifyMaintenanceChangedAsync();
            return Ok(updated);
        }
        catch (InvalidOperationException ex)
        {
            return MapDomainError(ex.Message);
        }
    }

    [HttpPost("downtime/{id:int}/status")]
    [RequirePermission("financial.maintenance", "fleet.shifts", "fleet.manage")]
    public async Task<IActionResult> TransitionDowntimeStatus(int id, [FromBody] TransitionDowntimeStatusDto dto)
    {
        try
        {
            bool ok = await _maintenanceService.TransitionDowntimeStatusAsync(id, dto.NewStatus, dto.Reason);
            if (!ok)
                return NotFound(new { message = "Vehicle downtime record not found." });

            var updated = await _maintenanceService.GetUnifiedDowntimeByIdAsync(id);
            await NotifyMaintenanceChangedAsync();
            return Ok(updated);
        }
        catch (InvalidOperationException ex)
        {
            return MapDomainError(ex.Message);
        }
    }

    [HttpPost]
    [RequirePermission("financial.maintenance")]
    public async Task<IActionResult> Create([FromBody] CreateMaintenanceDto dto)
    {
        try
        {
            var record = await _maintenanceService.CreateMaintenanceAsync(dto);
            await NotifyMaintenanceChangedAsync();
            return Ok(record);
        }
        catch (InvalidOperationException ex)
        {
            return MapDomainError(ex.Message);
        }
    }

    [HttpPut("{id:int}")]
    [RequirePermission("financial.maintenance")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateMaintenanceDto dto)
    {
        try
        {
            var effectiveDto = dto.Id == id ? dto : dto with { Id = id };
            var updated = await _maintenanceService.UpdateMaintenanceAsync(effectiveDto);
            await NotifyMaintenanceChangedAsync();
            return Ok(updated);
        }
        catch (InvalidOperationException ex)
        {
            return MapDomainError(ex.Message);
        }
    }

    [HttpPost("{id:int}/status")]
    [RequirePermission("financial.maintenance")]
    public async Task<IActionResult> TransitionStatus(int id, [FromBody] TransitionMaintenanceStatusDto dto)
    {
        try
        {
            bool ok = await _maintenanceService.TransitionStatusAsync(id, dto.NewStatus, dto.Reason);
            if (!ok)
                return NotFound(new { message = "Maintenance record not found." });

            var updated = await _maintenanceService.GetMaintenanceByIdAsync(id);
            await NotifyMaintenanceChangedAsync();
            return Ok(updated);
        }
        catch (InvalidOperationException ex)
        {
            return MapDomainError(ex.Message);
        }
    }

    [HttpDelete("{id:int}")]
    [RequirePermission("financial.maintenance")]
    public async Task<IActionResult> Delete(int id, [FromQuery] string? reason = null)
    {
        try
        {
            bool ok = await _maintenanceService.TransitionStatusAsync(
                id,
                MaintenanceStatus.Cancelled,
                string.IsNullOrWhiteSpace(reason) ? "Cancelled / deleted via Maintenance & Downtime API." : reason.Trim());
            if (!ok)
                return NotFound(new { message = "Maintenance record not found." });

            await NotifyMaintenanceChangedAsync();
            return Ok(new { success = true, id, status = "Cancelled" });
        }
        catch (InvalidOperationException ex)
        {
            return MapDomainError(ex.Message);
        }
    }

    [HttpDelete("downtime/{id:int}")]
    [RequirePermission("financial.maintenance", "fleet.shifts", "fleet.manage")]
    public async Task<IActionResult> DeleteDowntime(int id, [FromQuery] string? reason = null)
    {
        try
        {
            bool ok = await _maintenanceService.TransitionDowntimeStatusAsync(
                id,
                "Cancelled",
                string.IsNullOrWhiteSpace(reason) ? "Cancelled / deleted via Maintenance & Downtime API." : reason.Trim());
            if (!ok)
                return NotFound(new { message = "Vehicle downtime record not found." });

            await NotifyMaintenanceChangedAsync();
            return Ok(new { success = true, id, status = "Cancelled" });
        }
        catch (InvalidOperationException ex)
        {
            return MapDomainError(ex.Message);
        }
    }

    private bool HasMaintenanceFinancialPermission()
    {
        string? role = User?.FindFirstValue(ClaimTypes.Role);
        return string.IsNullOrEmpty(role) || RolePermissions.HasPermission(role, "financial.maintenance");
    }

    private IActionResult MapDomainError(string message)
    {
        if (message.Contains("closed accounting period", StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message });
        if (message.Contains("not found", StringComparison.OrdinalIgnoreCase))
            return NotFound(new { message });
        return BadRequest(new { message });
    }
}
