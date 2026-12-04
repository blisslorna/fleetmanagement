using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FleetLedger.Application.Interfaces;
using FleetLedger.Application.DTOs;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("financial.view", "financial.remittance")]
[Route("api/[controller]")]
public class AllocationsController(IPaymentAllocationService allocationService, FleetLedgerDbContext dbContext) : ControllerBase
{
    private readonly IPaymentAllocationService _allocationService = allocationService;
    private readonly FleetLedgerDbContext _dbContext = dbContext;

    [HttpGet]
    public async Task<IActionResult> GetAllocations(
        [FromQuery] int? vehicleId = null,
        [FromQuery] string? searchTerm = null,
        [FromQuery] System.DateTime? startDate = null,
        [FromQuery] System.DateTime? endDate = null,
        [FromQuery] int limit = 100)
    {
        var allocations = await QueryAllocationsAsync(vehicleId, searchTerm, startDate, endDate, limit);
        return Ok(allocations);
    }

    [HttpGet("export")]
    public async Task<IActionResult> ExportAllocationsCsv(
        [FromQuery] int? vehicleId = null,
        [FromQuery] string? searchTerm = null,
        [FromQuery] System.DateTime? startDate = null,
        [FromQuery] System.DateTime? endDate = null)
    {
        var list = await QueryAllocationsAsync(vehicleId, searchTerm, startDate, endDate, 1000);
        var csv = new System.Text.StringBuilder();
        csv.AppendLine("Allocation ID,Vehicle Registration,Driver,Remittance Date,Allocated Amount (KES),Source Reference,Status");
        foreach (var a in list)
        {
            csv.AppendLine($"\"{a.id}\",\"{a.vehicleRegistration}\",\"{a.driverName}\",\"{a.remittanceDate:yyyy-MM-dd}\",{a.allocatedAmount},\"{a.sourceReference}\",\"{a.status}\"");
        }
        var bytes = System.Text.Encoding.UTF8.GetBytes(csv.ToString());
        return File(bytes, "text/csv", $"FleetLedger_Allocations_{System.DateTime.UtcNow:yyyyMMdd_HHmmss}.csv");
    }

    private async Task<System.Collections.Generic.List<dynamic>> QueryAllocationsAsync(
        int? vehicleId,
        string? searchTerm,
        System.DateTime? startDate,
        System.DateTime? endDate,
        int limit)
    {
        var query = _dbContext.PaymentAllocations
            .AsNoTracking()
            .Include(a => a.DailyRemittance)
                .ThenInclude(r => r.Vehicle)
            .Include(a => a.DailyRemittance)
                .ThenInclude(r => r.Driver)
            .Include(a => a.Payment)
                .ThenInclude(p => p.BankTransaction)
            .AsQueryable();

        if (startDate.HasValue)
        {
            query = query.Where(a => a.DailyRemittance.RemittanceDate >= startDate.Value.Date);
        }

        if (endDate.HasValue)
        {
            query = query.Where(a => a.DailyRemittance.RemittanceDate <= endDate.Value.Date);
        }

        if (vehicleId.HasValue && vehicleId.Value > 0)
        {
            query = query.Where(a => a.DailyRemittance.VehicleId == vehicleId.Value);
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var term = searchTerm.Trim().ToLower();
            query = query.Where(a =>
                a.DailyRemittance.Vehicle.RegistrationNumber.ToLower().Contains(term) ||
                (a.DailyRemittance.Driver != null && a.DailyRemittance.Driver.FullName.ToLower().Contains(term)) ||
                (a.Payment != null && a.Payment.BankTransaction != null && a.Payment.BankTransaction.ExternalTransactionReference.ToLower().Contains(term)));
        }

        var results = await query
            .OrderByDescending(a => a.AllocationDate)
            .Take(limit > 0 ? limit : 100)
            .Select(a => new
            {
                id = a.Id,
                paymentId = a.PaymentId,
                vehicleId = a.DailyRemittance.VehicleId,
                vehicleRegistration = a.DailyRemittance.Vehicle.RegistrationNumber,
                driverName = a.DailyRemittance.Driver != null ? a.DailyRemittance.Driver.FullName : "Unassigned",
                remittanceDate = a.DailyRemittance.RemittanceDate,
                allocatedAmount = a.AllocatedAmount,
                sourceReference = a.Payment != null && a.Payment.BankTransaction != null ? a.Payment.BankTransaction.ExternalTransactionReference : "Cash/Direct",
                status = a.Status.ToString()
            })
            .ToListAsync();

        return results.Cast<dynamic>().ToList();
    }

    [HttpPost]
    [RequirePermission("financial.remittance")]
    public async Task<IActionResult> Allocate([FromBody] ManualAllocationRequest request)
    {
        var result = await _allocationService.AllocatePaymentAsync(request.PaymentId, request.DailyRemittanceId, request.Amount, request.Notes);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPost("preview")]
    public async Task<IActionResult> Preview([FromBody] AllocationPreviewRequestDto request)
    {
        var result = await _allocationService.PreviewAllocationAsync(request);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPost("specific-date")]
    [RequirePermission("financial.remittance")]
    public async Task<IActionResult> AllocateSpecificDate([FromBody] SpecificDateAllocationRequestDto request)
    {
        var result = await _allocationService.AllocateSpecificDateAsync(request);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPost("fifo")]
    [RequirePermission("financial.remittance")]
    public async Task<IActionResult> AllocateFifo([FromBody] FifoAllocationRequestDto request)
    {
        var result = await _allocationService.AllocateFifoAsync(request);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }

    [HttpPost("{id}/reallocate-date")]
    [RequirePermission("financial.remittance")]
    public async Task<IActionResult> ReallocateDate(int id, [FromBody] ReallocateDateRequest request)
    {
        var result = await _allocationService.ReallocatePaymentDateAsync(id, request.TargetDate, request.Reason);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        return Ok(result.Value);
    }
}

public class ManualAllocationRequest
{
    public int PaymentId { get; set; }
    public int DailyRemittanceId { get; set; }
    public decimal Amount { get; set; }
    public string? Notes { get; set; }
}

public class ReallocateDateRequest
{
    public DateTime TargetDate { get; set; }
    public string? Reason { get; set; }
}
