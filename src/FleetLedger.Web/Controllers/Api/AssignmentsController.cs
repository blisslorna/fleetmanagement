using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("fleet.view", "drivers.view", "fleet.shifts")]
[Route("api/[controller]")]
public class AssignmentsController(IDriverAssignmentService assignmentService) : ControllerBase
{
    private readonly IDriverAssignmentService _assignmentService = assignmentService;

    [HttpGet]
    public async Task<IActionResult> GetAssignments([FromQuery] int? vehicleId = null, [FromQuery] int? driverId = null, [FromQuery] bool? activeOnly = null)
    {
        var list = await _assignmentService.GetAllAssignmentsAsync(vehicleId, driverId, activeOnly);
        return Ok(list);
    }

    [HttpPost]
    [RequirePermission("fleet.shifts")]
    public async Task<IActionResult> CreateAssignment([FromBody] CreateAssignmentDto dto)
    {
        var result = await _assignmentService.CreateAssignmentAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPut("{id}")]
    [RequirePermission("fleet.shifts")]
    public async Task<IActionResult> UpdateAssignment(int id, [FromBody] UpdateAssignmentDto dto)
    {
        if (id != dto.AssignmentId) return BadRequest(new { message = "Assignment ID mismatch." });
        var result = await _assignmentService.UpdateAssignmentAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPost("{id}/cancel")]
    [RequirePermission("fleet.shifts")]
    public async Task<IActionResult> CancelAssignment(int id, [FromBody] CancelAssignmentDto dto)
    {
        if (id != dto.AssignmentId) return BadRequest(new { message = "Assignment ID mismatch." });
        var result = await _assignmentService.CancelAssignmentAsync(id, dto.Reason, dto.CancelledBy);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(new { success = true });
    }
}
