using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public class SearchController(
    IDriverService driverService,
    IVehicleService vehicleService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] string q)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Length < 2)
            return Ok(new { query = q, results = Array.Empty<object>() });

        q = q.Trim();

        var drivers = await SearchDriversAsync(q);
        var vehicles = await SearchVehiclesAsync(q);

        return Ok(new
        {
            query = q,
            drivers,
            vehicles
        });
    }

    private async Task<object> SearchDriversAsync(string q)
    {
        try
        {
            var drivers = await driverService.GetDriversAsync(searchTerm: q);
            return drivers
                .Take(5)
                .Select(d => new
                {
                    type = "driver",
                    id = d.Id,
                    label = d.FullName,
                    sub = $"{d.PhoneNumber} {(string.IsNullOrWhiteSpace(d.CurrentVehicleReg) ? "" : "• " + d.CurrentVehicleReg)}".Trim(),
                    section = "drivers"
                });
        }
        catch
        {
            return Array.Empty<object>();
        }
    }

    private async Task<object> SearchVehiclesAsync(string q)
    {
        try
        {
            var vehicles = await vehicleService.GetVehiclesAsync(searchTerm: q);
            return vehicles
                .Take(5)
                .Select(v => new
                {
                    type = "vehicle",
                    id = v.Id,
                    label = v.RegistrationNumber,
                    sub = $"{v.Make} {v.Model} {(string.IsNullOrWhiteSpace(v.CurrentDriverName) ? "" : "• " + v.CurrentDriverName)}".Trim(),
                    section = "vehicles"
                });
        }
        catch
        {
            return Array.Empty<object>();
        }
    }
}
