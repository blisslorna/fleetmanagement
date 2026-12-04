using System;
using System.Linq;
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
public class PrepaymentsController(
    IVehiclePrepaymentService prepaymentService,
    IDailyRemittanceService remittanceService,
    FleetLedgerDbContext dbContext) : ControllerBase
{
    private readonly IVehiclePrepaymentService _prepaymentService = prepaymentService;
    private readonly IDailyRemittanceService _remittanceService = remittanceService;
    private readonly FleetLedgerDbContext _dbContext = dbContext;

    [HttpGet]
    public async Task<IActionResult> GetLedger(
        [FromQuery] int? vehicleId = null,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] PrepaymentStatus? status = null)
    {
        var ledger = await _prepaymentService.GetPrepaymentLedgerAsync(vehicleId, fromDate, toDate, status);
        return Ok(ledger);
    }

    [HttpPost]
    [RequirePermission("financial.remittance")]
    public async Task<IActionResult> CreateFromPayment([FromBody] CreatePrepaymentRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var res = await _prepaymentService.CreatePrepaymentFromPaymentAsync(request, actor);
        if (!res.IsSuccess)
            return BadRequest(new { error = res.ErrorMessage });

        await _prepaymentService.AutoApplyAvailablePrepaymentsAsync(null, res.Value!.VehicleId, actor);
        return Ok(res.Value);
    }

    [HttpPost("allocate")]
    [RequirePermission("financial.remittance")]
    public async Task<IActionResult> Allocate([FromBody] AllocatePrepaymentRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var res = await _prepaymentService.AllocatePrepaymentToRemittanceAsync(request, actor);
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [HttpPost("mature")]
    [RequirePermission("financial.remittance", "accounting.manage")]
    public async Task<IActionResult> Mature([FromQuery] int? vehicleId = null)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var res = await _prepaymentService.MatureEligiblePrepaymentsAsync(null, vehicleId, actor);
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    [HttpPost("refund")]
    [RequirePermission("financial.void_expense", "financial.reverse_allocation")]
    public async Task<IActionResult> Refund([FromBody] RefundPrepaymentRequestDto request)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var res = await _prepaymentService.RefundPrepaymentAsync(request, actor);
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { error = res.ErrorMessage });
    }

    public record ConfirmSurplusRequest(int PaymentId, decimal Amount, DateTime NextOperatingDate);

    [HttpPost("confirm-surplus")]
    [RequirePermission("financial.remittance")]
    public async Task<IActionResult> ConfirmSurplusToTomorrow([FromBody] ConfirmSurplusRequest request)
    {
        if (request.Amount <= 0m)
            return BadRequest(new { error = "Surplus amount must be greater than zero." });

        string actor = User?.Identity?.Name ?? "Owner";
        var nextDate = request.NextOperatingDate.Date;

        var createRes = await _prepaymentService.CreatePrepaymentFromPaymentAsync(
            new CreatePrepaymentRequestDto(
                PaymentId: request.PaymentId,
                Amount: request.Amount,
                Notes: $"Surplus applied toward {nextDate:yyyy-MM-dd}",
                IdempotencyKey: $"SURPLUS_PREP:{request.PaymentId}:{nextDate:yyyyMMdd}"),
            actor);

        if (!createRes.IsSuccess)
            return BadRequest(new { error = createRes.ErrorMessage });

        var prep = createRes.Value!;
        await _remittanceService.GetOrCreateDailyRemittancesForDateAsync(nextDate);

        var nextRem = await _dbContext.DailyRemittances
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.VehicleId == prep.VehicleId
                                   && r.RemittanceDate == nextDate
                                   && r.Status != DailyRemittanceStatus.Exempted);

        if (nextRem != null)
        {
            await _prepaymentService.AllocatePrepaymentToRemittanceAsync(
                new AllocatePrepaymentRequestDto(
                    prep.Id,
                    nextRem.Id,
                    request.Amount,
                    $"SURPLUS_ALLOC:{prep.Id}:{nextRem.Id}"),
                actor);
        }

        return Ok(new
        {
            success = true,
            prepayment = prep,
            reservedForDate = nextDate.ToString("yyyy-MM-dd")
        });
    }
}
