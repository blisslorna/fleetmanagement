using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("financial.maintenance_view", "financial.maintenance")]
[Route("api/[controller]")]
public class MaintenanceController(IMaintenanceService maintenanceService) : ControllerBase
{
    private readonly IMaintenanceService _maintenanceService = maintenanceService;

    [HttpGet]
    public async Task<IActionResult> GetRecords([FromQuery] int? vehicleId = null)
    {
        var filter = new MaintenanceFilterDto { VehicleId = vehicleId };
        var list = await _maintenanceService.GetMaintenanceRecordsAsync(filter);
        return Ok(list);
    }

    [HttpGet("alerts")]
    public async Task<IActionResult> GetAlerts()
    {
        var alerts = await _maintenanceService.GetOverdueMaintenanceAlertsAsync();
        return Ok(alerts);
    }

    [HttpPost]
    [RequirePermission("financial.maintenance")]
    public async Task<IActionResult> Create([FromBody] CreateMaintenanceDto dto)
    {
        var record = await _maintenanceService.CreateMaintenanceAsync(dto);
        return Ok(record);
    }
}
