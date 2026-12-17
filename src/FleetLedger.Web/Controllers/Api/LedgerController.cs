using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.Web.Controllers.Api;

[ApiController]
[Authorize(Roles = "Owner")]
[Route("api/ledger")]
public class LedgerController(
    ILedgerReversalService ledgerReversalService,
    IFleetPushService? pushService = null) : ControllerBase
{
    private readonly ILedgerReversalService _ledgerReversalService = ledgerReversalService;
    private readonly IFleetPushService? _pushService = pushService;

    /// <summary>
    /// Previews a financial/remittance reversal and indicates whether the counter-entry
    /// will post on the original date or today's EAT date due to period closure.
    /// </summary>
    [HttpGet("{entryId:int}/reverse-preview")]
    public async Task<IActionResult> PreviewReverse(
        int entryId,
        [FromQuery] string? entryType = "JournalEntry",
        [FromQuery] DateOnly? effectiveDate = null)
    {
        var result = await _ledgerReversalService.PreviewLedgerReversalAsync(entryId, entryType, effectiveDate);
        if (!result.IsSuccess)
            return BadRequest(new { success = false, message = result.ErrorMessage });

        return Ok(result.Value);
    }

    /// <summary>
    /// Owner-controlled, auditable reversal of a financial, remittance, expense, bank allocation,
    /// or loan repayment entry without deleting history or mutating closed accounting periods.
    /// </summary>
    [HttpPost("{entryId:int}/reverse")]
    public async Task<IActionResult> ReverseEntry(int entryId, [FromBody] LedgerReverseRequestDto request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Reason))
            return BadRequest(new { success = false, message = "A plain-English reason is required to reverse a financial entry." });

        string actor = User?.Identity?.Name ?? "Owner";
        var result = await _ledgerReversalService.ReverseLedgerEntryAsync(entryId, request, actor);
        if (!result.IsSuccess)
        {
            if (result.ErrorMessage?.Contains("not found", StringComparison.OrdinalIgnoreCase) == true)
                return NotFound(new { success = false, message = result.ErrorMessage });
            return BadRequest(new { success = false, message = result.ErrorMessage });
        }

        if (_pushService != null)
        {
            await _pushService.PushDashboardUpdateAsync();
            await _pushService.PushRemittanceUpdateAsync();
            await _pushService.PushBankReconUpdateAsync();
        }

        return Ok(result.Value);
    }
}
