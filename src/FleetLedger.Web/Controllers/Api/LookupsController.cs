using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Route("api/lookups")]
[Authorize]
public class LookupsController(IFleetLookupService lookupService) : ControllerBase
{
    private readonly IFleetLookupService _lookupService = lookupService;

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> GetAllGrouped([FromQuery] bool activeOnly = true)
    {
        var result = await _lookupService.GetAllLookupsGroupedAsync(activeOnly);
        return Ok(result);
    }

    [HttpGet("{category}")]
    [AllowAnonymous]
    public async Task<IActionResult> GetByCategory(string category, [FromQuery] bool activeOnly = true)
    {
        var items = await _lookupService.GetLookupsByCategoryAsync(category, activeOnly);
        return Ok(items);
    }

    [HttpPost]
    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("fleet.manage", "admin.settings")]
    public async Task<IActionResult> Create([FromBody] CreateFleetLookupItemDto dto)
    {
        string user = User.Identity?.Name ?? "Admin";
        var result = await _lookupService.CreateLookupItemAsync(dto, user);
        if (!result.IsSuccess)
            return BadRequest(new { success = false, message = result.ErrorMessage });

        return Ok(new { success = true, item = result.Value });
    }

    [HttpPut("{id}")]
    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("fleet.manage", "admin.settings")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateFleetLookupItemDto dto)
    {
        if (id != dto.Id)
            return BadRequest(new { success = false, message = "ID mismatch." });

        string user = User.Identity?.Name ?? "Admin";
        var result = await _lookupService.UpdateLookupItemAsync(dto, user);
        if (!result.IsSuccess)
            return BadRequest(new { success = false, message = result.ErrorMessage });

        return Ok(new { success = true, item = result.Value });
    }

    [HttpPost("{id}/toggle-status")]
    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("fleet.manage", "admin.settings")]
    public async Task<IActionResult> ToggleStatus(int id)
    {
        string user = User.Identity?.Name ?? "Admin";
        var result = await _lookupService.ToggleLookupStatusAsync(id, user);
        if (!result.IsSuccess)
            return BadRequest(new { success = false, message = result.ErrorMessage });

        return Ok(new { success = true, isActive = result.Value });
    }

    [HttpDelete("{id}")]
    [Authorize(Roles = "Owner,Admin")]
    [RequirePermission("fleet.manage", "admin.settings")]
    public async Task<IActionResult> Delete(int id)
    {
        string user = User.Identity?.Name ?? "Admin";
        var result = await _lookupService.DeleteLookupItemAsync(id, user);
        if (!result.IsSuccess)
            return BadRequest(new { success = false, message = result.ErrorMessage });

        return Ok(new { success = true });
    }
}
