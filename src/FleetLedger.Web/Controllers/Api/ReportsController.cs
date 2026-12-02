using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Route("api/[controller]")]
public class ReportsController(IReportService reportService) : ControllerBase
{
    private readonly IReportService _reportService = reportService;

    [HttpGet("fleet-pnl")]
    public async Task<IActionResult> GetFleetPnl([FromQuery] DateTime? startDate = null, [FromQuery] DateTime? endDate = null)
    {
        DateTime start = startDate ?? new DateTime(2000, 1, 1);
        DateTime end = endDate ?? DateTime.UtcNow.Date;

        var result = await _reportService.GetFleetProfitLossSummaryAsync(start, end);
        return Ok(result);
    }

    [HttpGet("vehicle-pnl/{vehicleId}")]
    public async Task<IActionResult> GetVehiclePnl(int vehicleId, [FromQuery] DateTime? startDate = null, [FromQuery] DateTime? endDate = null)
    {
        DateTime start = startDate ?? new DateTime(2000, 1, 1);
        DateTime end = endDate ?? DateTime.UtcNow.Date;

        var result = await _reportService.GetVehicleProfitLossAsync(vehicleId, start, end);
        return Ok(result);
    }

    [HttpGet("driver-scorecards")]
    public async Task<IActionResult> GetDriverScorecards([FromQuery] DateTime? startDate = null, [FromQuery] DateTime? endDate = null, [FromQuery] int? driverId = null)
    {
        DateTime start = startDate ?? new DateTime(2000, 1, 1);
        DateTime end = endDate ?? DateTime.UtcNow.Date;

        var result = await _reportService.GetDriverComplianceScorecardsAsync(start, end, driverId);
        return Ok(result);
    }

    [HttpPost("export")]
    public async Task<IActionResult> ExportReport([FromBody] ExportRequestDto request)
    {
        var exportResult = await _reportService.ExportReportAsync(request);
        if (!System.IO.File.Exists(exportResult.FilePath))
        {
            return NotFound(new { message = "Export file could not be generated." });
        }

        byte[] bytes = await System.IO.File.ReadAllBytesAsync(exportResult.FilePath);
        return File(bytes, exportResult.ContentType, exportResult.FileName);
    }
}
