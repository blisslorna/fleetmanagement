using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Route("api/[controller]")]
public class RoutesController(IRouteService routeService) : ControllerBase
{
    private readonly IRouteService _routeService = routeService;

    [HttpGet]
    public async Task<IActionResult> GetRoutes([FromQuery] string? searchTerm = null)
    {
        var list = await _routeService.GetRoutesAsync(searchTerm);
        return Ok(list);
    }

    [HttpPost]
    public async Task<IActionResult> CreateRoute([FromBody] CreateRouteDto dto)
    {
        var result = await _routeService.CreateRouteAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }
}
