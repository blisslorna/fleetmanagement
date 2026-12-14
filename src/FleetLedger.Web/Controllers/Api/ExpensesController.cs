using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Domain.Enums;
using FleetLedger.Web.Security;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize]
[RequirePermission("financial.expense_view", "financial.expense")]
[Route("api/[controller]")]
public class ExpensesController(
    IExpenseService expenseService,
    IReversalService reversalService,
    IFleetPushService? pushService = null) : ControllerBase
{
    private readonly IExpenseService _expenseService = expenseService;
    private readonly IReversalService _reversalService = reversalService;
    private readonly IFleetPushService? _pushService = pushService;

    private async Task NotifyExpenseChangedAsync()
    {
        if (_pushService == null) return;
        try
        {
            await _pushService.PushExpenseUpdateAsync();
            await _pushService.PushDashboardUpdateAsync();
        }
        catch { /* Best-effort realtime push */ }
    }

    [HttpGet]
    public async Task<IActionResult> GetExpenses(
        [FromQuery] DateTime? startDate = null,
        [FromQuery] DateTime? endDate = null,
        [FromQuery] int? vehicleId = null,
        [FromQuery] ExpenseScope? scope = null,
        [FromQuery] ExpenseCategory? category = null)
    {
        var filter = new ExpenseFilterDto
        {
            StartDate = startDate,
            EndDate = endDate,
            VehicleId = vehicleId,
            Scope = scope,
            Category = category
        };

        var list = await _expenseService.GetExpensesAsync(filter);
        return Ok(list);
    }

    [RequirePermission("financial.expense")]
    [HttpPost]
    public async Task<IActionResult> RecordExpense([FromBody] CreateExpenseDto dto)
    {
        var result = await _expenseService.RecordExpenseAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        await NotifyExpenseChangedAsync();
        return Ok(result.Value);
    }

    [RequirePermission("financial.expense")]
    [HttpPost("split")]
    public async Task<IActionResult> RecordSplitExpense([FromBody] CreateSplitExpenseDto dto)
    {
        var result = await _expenseService.RecordSplitExpenseAsync(dto);
        if (!result.IsSuccess) return BadRequest(new { message = result.ErrorMessage });
        await NotifyExpenseChangedAsync();
        return Ok(result.Value);
    }

    [RequirePermission("financial.void_expense")]
    [HttpPost("{id:int}/reverse-mode")]
    public async Task<IActionResult> ReverseWithMode(int id, [FromBody] ExpenseReversalModeRequest body)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        if (string.IsNullOrWhiteSpace(body.Reason))
            return BadRequest(new { message = "Reversal reason is required." });

        if (body.ReversalMode == ExpenseReversalMode.ActualSupplierRefund)
        {
            decimal refundAmt = body.RefundAmount ?? 0m;
            if (refundAmt <= 0m)
                return BadRequest(new { message = "Refund amount must be greater than zero for an actual supplier refund." });

            var refRes = await _reversalService.RecordSupplierRefundAsync(new SupplierRefundRequestDto(
                ExpenseId: id,
                RefundAmount: refundAmt,
                ReasonCategory: ReversalReasonCategory.SupplierRefund,
                ReasonDescription: body.Reason.Trim(),
                IdempotencyKey: body.IdempotencyKey ?? $"EXP_SR:{id}:{Guid.NewGuid():N}",
                RefundDate: body.RefundDate,
                ReferenceNumber: body.ReferenceNumber,
                InitiatedBy: actor));
            if (refRes.IsSuccess) await NotifyExpenseChangedAsync();
            return refRes.IsSuccess ? Ok(refRes.Value) : BadRequest(new { message = refRes.ErrorMessage });
        }

        var voidRes = await _expenseService.VoidExpenseAsync(new VoidExpenseDto(id, body.Reason.Trim(), actor, body.ReversalMode));
        if (voidRes.IsSuccess) await NotifyExpenseChangedAsync();
        return voidRes.IsSuccess ? Ok(new { success = true, mode = body.ReversalMode.ToString() }) : BadRequest(new { message = voidRes.ErrorMessage });
    }

    [RequirePermission("financial.expense")]
    [HttpPost("{id:int}/settle")]
    public async Task<IActionResult> SettleCreditExpense(int id, [FromBody] SettleCreditExpenseBody body)
    {
        string actor = User?.Identity?.Name ?? "Owner";
        var res = await _expenseService.SettleCreditExpenseAsync(new SettleCreditExpenseDto(
            ExpenseId: id,
            PaymentMethod: body.PaymentMethod,
            PaymentDate: body.PaymentDate ?? DateTime.UtcNow.Date,
            Reference: body.Reference,
            PaidBy: actor));
        if (res.IsSuccess) await NotifyExpenseChangedAsync();
        return res.IsSuccess ? Ok(res.Value) : BadRequest(new { message = res.ErrorMessage });
    }
}

public record SettleCreditExpenseBody(
    string PaymentMethod,
    DateTime? PaymentDate = null,
    string? Reference = null
);

public record ExpenseReversalModeRequest(
    ExpenseReversalMode ReversalMode,
    string Reason,
    decimal? RefundAmount = null,
    DateTime? RefundDate = null,
    string? ReferenceNumber = null,
    string? IdempotencyKey = null
);
